#import <Foundation/Foundation.h>
#import <CoreVideo/CoreVideo.h>
#import <CoreML/CoreML.h>

@interface YoloCoreMLBridgeObjC : NSObject
+ (instancetype)shared;
- (BOOL)loadModelsWithStockPath:(NSString *)stockPath customPath:(NSString *)customPath;
- (NSArray<NSNumber *> *)runInferenceWithPixelBuffer:(CVPixelBufferRef)pixelBuffer isCustom:(BOOL)isCustom;
@end

@implementation YoloCoreMLBridgeObjC {
    MLModel *_stockModel;
    MLModel *_customModel;
}

+ (instancetype)shared {
    static YoloCoreMLBridgeObjC *instance = nil;
    static dispatch_once_t onceToken;
    dispatch_once(&onceToken, ^{
        instance = [[YoloCoreMLBridgeObjC alloc] init];
    });
    return instance;
}

- (BOOL)loadModelsWithStockPath:(NSString *)stockPath customPath:(NSString *)customPath {
    NSError *error = nil;
    NSURL *stockURL = [NSURL fileURLWithPath:stockPath];
    NSURL *customURL = [NSURL fileURLWithPath:customPath];

    MLModelConfiguration *config = [[MLModelConfiguration alloc] init];
    if (@available(iOS 16.0, *)) {
        config.computeUnits = MLComputeUnitsCPUAndNeuralEngine;
    } else {
        config.computeUnits = MLComputeUnitsCPUAndGPU;
    }

    _stockModel = [MLModel modelWithContentsOfURL:stockURL configuration:config error:&error];
    if (error) {
        NSLog(@"[YoloCoreMLBridge] stock 모델 로드 실패: %@", error);
        return NO;
    }

    _customModel = [MLModel modelWithContentsOfURL:customURL configuration:config error:&error];
    if (error) {
        NSLog(@"[YoloCoreMLBridge] custom 모델 로드 실패: %@", error);
        return NO;
    }

    return YES;
}

- (NSArray<NSNumber *> *)runInferenceWithPixelBuffer:(CVPixelBufferRef)pixelBuffer isCustom:(BOOL)isCustom {
    MLModel *model = isCustom ? _customModel : _stockModel;
    if (!model) {
        NSLog(@"[YoloCoreMLBridge] 모델이 로드되지 않음");
        return @[];
    }

    NSError *error = nil;
    MLFeatureValue *imageFeature = [MLFeatureValue featureValueWithPixelBuffer:pixelBuffer];
    MLDictionaryFeatureProvider *input = [[MLDictionaryFeatureProvider alloc] initWithDictionary:@{@"image": imageFeature} error:&error];
    if (error) {
        NSLog(@"[YoloCoreMLBridge] 입력 생성 실패: %@", error);
        return @[];
    }

    id<MLFeatureProvider> output = [model predictionFromFeatures:input error:&error];
    if (error) {
        NSLog(@"[YoloCoreMLBridge] 추론 실패: %@", error);
        return @[];
    }

    NSString *outputName = model.modelDescription.outputDescriptionsByName.allKeys.firstObject;
    MLFeatureValue *outputValue = [output featureValueForName:outputName];
    MLMultiArray *multiArray = outputValue.multiArrayValue;

    NSMutableArray<NSNumber *> *result = [NSMutableArray arrayWithCapacity:multiArray.count];
    for (NSInteger i = 0; i < multiArray.count; i++) {
        [result addObject:multiArray[i]];
    }
    return result;
}

@end

extern "C" {

    bool _YoloCoreML_LoadModels(const char* stockPath, const char* customPath) {
        NSString *stock = [NSString stringWithUTF8String:stockPath];
        NSString *custom = [NSString stringWithUTF8String:customPath];
        return [[YoloCoreMLBridgeObjC shared] loadModelsWithStockPath:stock customPath:custom];
    }

    int _YoloCoreML_RunInference(unsigned char* pixelData, int width, int height, bool isCustom, float* resultOut, int resultCapacity) {
        CVPixelBufferRef pixelBuffer = NULL;
        CVReturn status = CVPixelBufferCreate(kCFAllocatorDefault, width, height, kCVPixelFormatType_32BGRA, NULL, &pixelBuffer);

        if (status != kCVReturnSuccess || pixelBuffer == NULL) {
            NSLog(@"[YoloCoreMLBridge] CVPixelBufferCreate 실패, status=%d", status);
            return 0;
        }

        CVPixelBufferLockBaseAddress(pixelBuffer, 0);
        unsigned char *baseAddress = (unsigned char *)CVPixelBufferGetBaseAddress(pixelBuffer);

        // RGBA(Unity) -> BGRA(CoreML 지원 포맷) 채널 순서 변환하며 복사
        int pixelCount = width * height;
        for (int i = 0; i < pixelCount; i++) {
            unsigned char r = pixelData[i * 4 + 0];
            unsigned char g = pixelData[i * 4 + 1];
            unsigned char b = pixelData[i * 4 + 2];
            unsigned char a = pixelData[i * 4 + 3];

            baseAddress[i * 4 + 0] = b;
            baseAddress[i * 4 + 1] = g;
            baseAddress[i * 4 + 2] = r;
            baseAddress[i * 4 + 3] = a;
        }

        CVPixelBufferUnlockBaseAddress(pixelBuffer, 0);

        NSArray<NSNumber *> *result = [[YoloCoreMLBridgeObjC shared] runInferenceWithPixelBuffer:pixelBuffer isCustom:isCustom];

        CVPixelBufferRelease(pixelBuffer);

        int count = MIN((int)[result count], resultCapacity);
        for (int i = 0; i < count; i++) {
            resultOut[i] = [result[i] floatValue];
        }
        return count;
    }
}